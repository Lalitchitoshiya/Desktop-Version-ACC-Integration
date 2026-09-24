# Runs only mock networks and transport. No WSApplication, APS or ACC calls.
require_relative 'typed_import_checks'
require_relative 'import_worker'
require 'tmpdir'
module CCTechWorkerChecks
  Response=Struct.new(:code,:body) do
    def read_body; yield body; end
  end
  class Http
    attr_accessor :current,:plan,:source,:claims,:reports,:refuse,:tamper,:job_body
    def initialize
      @source='worker fixture'; @claims=0;@reports=0
      rows=[{'table'=>'wn_node','values'=>{'node_id'=>'N1','x'=>0.0,'y'=>1.0,'z'=>2.0}}]
      @plan=JSON.generate({'mappingVersion'=>'wspro-structured-v3','state'=>'PreflightPassed','blockers'=>[],
        'unitsPolicy'=>'Native units and CRS explicitly confirmed for this source and target',
        'sourceSha256'=>Digest::SHA256.hexdigest(@source).upcase,'rows'=>rows})
      @current={'jobId'=>'job-fixture','state'=>'Preflighting','planHash'=>Digest::SHA256.hexdigest(@plan).upcase,
        'sourceHash'=>Digest::SHA256.hexdigest(@source).upcase,'target'=>CCTechTargetInspection.identity(CCTechImportChecks::App.new(''))}
    end
    def request(req)
      path=req.path; body=''
      if path.end_with?('/import-job'); body=@job_body.nil? ? JSON.generate(@current) : @job_body
      elsif path.include?('/import-plan/'); body=@plan
      elsif path.include?('/import-source/'); body=@tamper ? 'changed' : @source
      elsif path.end_with?('/import-preflight')
        reply=JSON.parse(req.body);@current['state']=reply['blockers'].empty? ? 'Ready' : 'Blocked'
      elsif path.end_with?('/import-claim')
        @claims+=1;@current['state']='Claimed'
        body=JSON.generate({'execute'=>!@refuse,'claimId'=>'claim-fixture'})
      elsif path.end_with?('/import-result')
        @reports+=1;@current['state']=JSON.parse(req.body)['state']
      else;raise 'Unexpected route'
      end
      response=Response.new('200',body)
      block_given? ? yield(response) : response
    end
  end
  def self.run
    count=0;check=lambda{|ok,msg|raise msg unless ok;puts "PASS: #{msg}";count+=1}
    root=Dir.mktmpdir('cctech-mock-import-') # Preserve mock result as test evidence.
    begin
      http=Http.new;app=CCTechImportChecks::App.new('')
      worker=CCTechImportWorker.new(http,'fixture','request-fixture','owner',app,root)
      ['', '   ', 'null'].each do |body|
        http.job_body=body
        check.call(worker.tick.nil? && app.current_network.begins==0,"Idle job response #{body.inspect} waits without writes")
      end
      ['broken', '{}', '[]'].each do |body|
        http.job_body=body
        rejected=false
        begin;worker.tick;rescue RuntimeError;rejected=true;end
        check.call(rejected && app.current_network.begins==0,'Malformed job response fails without writes')
      end
      http.job_body=nil
      worker.tick
      check.call(http.current['state']=='Ready'&&app.current_network.begins==0,'Worker preflight never writes')
      http.current['state']='Confirmed';state=worker.tick
      check.call(state=='Committed'&&http.claims==1&&http.reports==1&&app.current_network.begins==2&&app.current_network.rollbacks==1,'Worker qualifies rollback and commits once')
      saved=JSON.parse(File.read(File.join(root,'import-result-request-fixture.json')))
      check.call(saved['state']=='Committed'&&saved['claimId']=='claim-fixture','Worker persists claimed result before delivery')
      worker.tick
      check.call(http.claims==1&&app.current_network.commits==1,'Worker cannot replay terminal job')
      http=Http.new;http.refuse=true;app=CCTechImportChecks::App.new('')
      worker=CCTechImportWorker.new(http,'fixture','refused','owner',app,root);worker.tick;http.current['state']='Confirmed'
      begin;worker.tick;rescue RuntimeError;end
      worker.tick
      check.call(app.current_network.begins==0&&http.claims==1,'Refused/lost execute grant never starts writes')
      http=Http.new;http.tamper=true;app=CCTechImportChecks::App.new('')
      worker=CCTechImportWorker.new(http,'fixture','tampered','owner',app,root);worker.tick
      check.call(http.current['state']=='Blocked'&&app.current_network.begins==0,'Worker rejects changed source bytes')
    end
    puts "#{count} worker checks passed; no real WS Pro data modified."
  end
end
CCTechWorkerChecks.run
